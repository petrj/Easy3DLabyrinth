using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;
using ISilkWindow = Silk.NET.Windowing.IWindow;

namespace MauiSilkOpenGL.OpenGL;

internal sealed unsafe class LaboratoryGlRenderer : IDisposable
{
    private const TextureParameterName TextureMaxAnisotropy = (TextureParameterName)0x84FE;
    private const GetPName MaxTextureMaxAnisotropy = (GetPName)0x84FF;

    private readonly GL _gl;
    private readonly LaboratoryModel _laboratory;
    private readonly GraphicsQualitySettings _quality;
    private readonly float _anisotropy;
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
    private readonly int _skinMetallicLocation;
    private readonly int _skinNormalScaleLocation;
    private readonly int _skinOcclusionStrengthLocation;
    private readonly int _skinSurfaceKindLocation;
    private readonly int _skinCameraPosLocation;
    private readonly int _skinShaderQualityLocation;
    private readonly int _skinTextureLocation;
    private readonly int _skinNormalTextureLocation;
    private readonly int _skinMetallicRoughnessTextureLocation;
    private readonly int _skinOcclusionTextureLocation;
    private readonly int _skinUseTextureLocation;
    private readonly int _skinUseNormalMapLocation;
    private readonly int _skinUseMetallicRoughnessMapLocation;
    private readonly int _skinUseOcclusionMapLocation;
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
        _anisotropy = MathF.Min(_quality.MaxAnisotropy, QueryMaxAnisotropy());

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
        _skinMetallicLocation = _gl.GetUniformLocation(_skinProgram, "uMetallic");
        _skinNormalScaleLocation = _gl.GetUniformLocation(_skinProgram, "uNormalScale");
        _skinOcclusionStrengthLocation = _gl.GetUniformLocation(_skinProgram, "uOcclusionStrength");
        _skinSurfaceKindLocation = _gl.GetUniformLocation(_skinProgram, "uSurfaceKind");
        _skinCameraPosLocation = _gl.GetUniformLocation(_skinProgram, "uCameraPos");
        _skinShaderQualityLocation = _gl.GetUniformLocation(_skinProgram, "uShaderQuality");
        _skinTextureLocation = _gl.GetUniformLocation(_skinProgram, "uTexture");
        _skinNormalTextureLocation = _gl.GetUniformLocation(_skinProgram, "uNormalTexture");
        _skinMetallicRoughnessTextureLocation = _gl.GetUniformLocation(_skinProgram, "uMetallicRoughnessTexture");
        _skinOcclusionTextureLocation = _gl.GetUniformLocation(_skinProgram, "uOcclusionTexture");
        _skinUseTextureLocation = _gl.GetUniformLocation(_skinProgram, "uUseTexture");
        _skinUseNormalMapLocation = _gl.GetUniformLocation(_skinProgram, "uUseNormalMap");
        _skinUseMetallicRoughnessMapLocation = _gl.GetUniformLocation(_skinProgram, "uUseMetallicRoughnessMap");
        _skinUseOcclusionMapLocation = _gl.GetUniformLocation(_skinProgram, "uUseOcclusionMap");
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
            _gl.Uniform1(_skinMetallicRoughnessTextureLocation, 2);
            _gl.Uniform1(_skinOcclusionTextureLocation, 3);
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
                var useMrMap = _quality.UsePbrMaps && batch.MetallicRoughnessTexture != null && _textures.ContainsKey(batch.MetallicRoughnessTexture);
                var useOccMap = _quality.UsePbrMaps && batch.OcclusionTexture != null && _textures.ContainsKey(batch.OcclusionTexture);
                _gl.Uniform1(_skinUseTextureLocation, useTexture ? 1 : 0);
                _gl.Uniform1(_skinUseNormalMapLocation, useNormalMap ? 1 : 0);
                _gl.Uniform1(_skinUseMetallicRoughnessMapLocation, useMrMap ? 1 : 0);
                _gl.Uniform1(_skinUseOcclusionMapLocation, useOccMap ? 1 : 0);
                _gl.Uniform1(_skinAlphaModeLocation, alphaMode);
                _gl.Uniform3(_skinColorFactorLocation, batch.ColorFactor.X, batch.ColorFactor.Y, batch.ColorFactor.Z);
                _gl.Uniform1(_skinAlphaFactorLocation, batch.AlphaFactor);
                _gl.Uniform3(_skinEmissiveFactorLocation, batch.EmissiveFactor.X, batch.EmissiveFactor.Y, batch.EmissiveFactor.Z);
                _gl.Uniform1(_skinRoughnessLocation, batch.RoughnessFactor);
                _gl.Uniform1(_skinMetallicLocation, batch.MetallicFactor);
                _gl.Uniform1(_skinNormalScaleLocation, batch.NormalScale);
                _gl.Uniform1(_skinOcclusionStrengthLocation, batch.OcclusionStrength);
                _gl.Uniform1(_skinSurfaceKindLocation, (int)batch.SurfaceKind);
                if (batch.Texture != null)
                {
                    _gl.ActiveTexture(TextureUnit.Texture0);
                    _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.Texture]);
                }
                if (useNormalMap)
                {
                    _gl.ActiveTexture(TextureUnit.Texture1);
                    _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.NormalTexture!]);
                }
                if (useMrMap)
                {
                    _gl.ActiveTexture(TextureUnit.Texture2);
                    _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.MetallicRoughnessTexture!]);
                }
                if (useOccMap)
                {
                    _gl.ActiveTexture(TextureUnit.Texture3);
                    _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.OcclusionTexture!]);
                }
                if (useNormalMap || useMrMap || useOccMap)
                    _gl.ActiveTexture(TextureUnit.Texture0);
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
            {
                _gl.GenerateMipmap(TextureTarget.Texture2D);
                if (_anisotropy > 1f)
                    _gl.TexParameter(TextureTarget.Texture2D, TextureMaxAnisotropy, _anisotropy);
            }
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
        if (_anisotropy > 1f)
            _gl.TexParameter(TextureTarget.Texture2D, TextureMaxAnisotropy, _anisotropy);
        _textures.Add(name, texture);
    }

    private float QueryMaxAnisotropy()
    {
        try
        {
            if (!_gl.IsExtensionPresent("GL_EXT_texture_filter_anisotropic") &&
                !_gl.IsExtensionPresent("GL_ARB_texture_filter_anisotropic"))
                return 1f;
            _gl.GetFloat(MaxTextureMaxAnisotropy, out var maxAniso);
            return float.IsFinite(maxAniso) && maxAniso >= 1f ? maxAniso : 1f;
        }
        catch
        {
            return 1f;
        }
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
in vec2 vTexCoord;
in vec3 vWorldPos;
in vec3 vWorldNormal;
out vec4 FragColor;

const float PI = 3.14159265359;

vec3 perturbNormal(vec3 N, vec3 p, vec2 uv, float scale) {
    vec3 mapN = texture(uNormalTexture, uv).xyz * 2.0 - 1.0;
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
    return a2 / (PI * denom * denom + 1e-6);
}

float geometrySchlickGGX(float ndv, float roughness) {
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return ndv / (ndv * (1.0 - k) + k + 1e-6);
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
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

void main() {
    vec4 texel = uUseTexture
        ? (uShaderQuality >= 3 ? texture(uTexture, vTexCoord, -0.35) : texture(uTexture, vTexCoord))
        : vec4(1.0);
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
        N = perturbNormal(N, vWorldPos, vTexCoord, uNormalScale);
    }

    vec3 toCamera = uCameraPos - vWorldPos;
    float viewDist = length(toCamera);
    vec3 V = toCamera / max(viewDist, 1e-5);

    float roughness = uRoughness;
    float metallic = uMetallic;
    if (uShaderQuality >= 2 && uUseMetallicRoughnessMap) {
        vec4 mrSample = texture(uMetallicRoughnessTexture, vTexCoord);
        roughness *= mrSample.g;
        metallic *= mrSample.b;
    }
    roughness = clamp(roughness, 0.05, 1.0);
    metallic = clamp(metallic, 0.0, 1.0);

    float ao = 1.0;
    if (uShaderQuality >= 2 && uUseOcclusionMap) {
        ao = mix(1.0, texture(uOcclusionTexture, vTexCoord).r, uOcclusionStrength);
    }

    const vec3 fillLightDir = vec3(0.6196, 0.3943, -0.6759);

    if (uShaderQuality >= 3) {
        if (uSurfaceKind == 1 && !uUseNormalMap) {
            N = applyMicroSkinNormal(N, vWorldPos, viewDist);
        }

        vec3 albedo = pow(max(baseAlbedo, vec3(1e-6)), vec3(2.2));
        vec3 emissive = pow(max(uEmissiveFactor, vec3(1e-6)), vec3(2.2));
        vec3 F0 = mix(vec3(0.04), albedo, metallic);
        if (uSurfaceKind == 1)
            F0 = vec3(0.028);

        const vec3 rimLightDir = vec3(0.1997, 0.5193, -0.8309);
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
        FragColor = vec4(lit, uAlphaMode == 2 ? alpha : 1.0);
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
