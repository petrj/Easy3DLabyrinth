using System.Numerics;
using Silk.NET.OpenGL;
using ISilkWindow = Silk.NET.Windowing.IWindow;

namespace MauiSilkOpenGL.OpenGL;

internal sealed unsafe class LaboratoryGlRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly LaboratoryModel _laboratory;
    private readonly uint _vao;
    private readonly uint _vbo;
    private readonly uint _program;
    private readonly int _viewLocation;
    private readonly int _projectionLocation;
    private readonly int _textureLocation;
    private readonly int _useTextureLocation;
    private readonly int _transparentLocation;
    private readonly Dictionary<string, uint> _textures = new(StringComparer.Ordinal);
    private readonly LaboratoryMeshBatch[] _batches;

    public LaboratoryGlRenderer(GL gl, LaboratoryModel laboratory)
    {
        _gl = gl;
        _laboratory = laboratory;
        var mesh = LaboratoryScene.CreateMesh();
        _batches = mesh.Batches;
        _program = CreateProgram();
        _viewLocation = _gl.GetUniformLocation(_program, "uView");
        _projectionLocation = _gl.GetUniformLocation(_program, "uProjection");
        _textureLocation = _gl.GetUniformLocation(_program, "uTexture");
        _useTextureLocation = _gl.GetUniformLocation(_program, "uUseTexture");
        _transparentLocation = _gl.GetUniformLocation(_program, "uTransparent");
        _vao = _gl.GenVertexArray();
        _vbo = _gl.GenBuffer();
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        const uint stride = 8 * sizeof(float);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, stride, (void*)(5 * sizeof(float)));
        _gl.EnableVertexAttribArray(2);
        _gl.BindVertexArray(0);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        fixed (float* data = mesh.Vertices)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(mesh.Vertices.Length * sizeof(float)), data, BufferUsageARB.StaticDraw);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);
        LoadTextures(mesh.CharacterTextures);
    }

    public void Render(ISilkWindow window)
    {
        _gl.Disable(EnableCap.CullFace);
        var snapshot = _laboratory.CreateSnapshot();
        var yaw = snapshot.Yaw * (MathF.PI / 180f);
        var pitch = snapshot.Pitch * (MathF.PI / 180f);
        var cosPitch = MathF.Cos(pitch);
        var camera = new Vector3(snapshot.Position.X, LaboratoryScene.PlayerEyeHeight, snapshot.Position.Y);
        var target = camera + new Vector3(MathF.Sin(yaw) * cosPitch, MathF.Sin(pitch), MathF.Cos(yaw) * cosPitch);
        var view = Matrix4x4.CreateLookAt(camera, target, Vector3.UnitY);
        var size = window.FramebufferSize;
        var aspect = size.X > 0 && size.Y > 0 ? (float)size.X / size.Y : 1f;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, aspect, 0.1f, 100f);

        _gl.UseProgram(_program);
        _gl.BindVertexArray(_vao);
        _gl.UniformMatrix4(_viewLocation, 1, false, (float*)&view);
        _gl.UniformMatrix4(_projectionLocation, 1, false, (float*)&projection);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.Uniform1(_textureLocation, 0);
        foreach (var batch in _batches.Where(batch => !batch.Transparent))
            DrawBatch(batch);

        var transparentBatches = _batches.Where(batch => batch.Transparent).ToArray();
        if (transparentBatches.Length > 0)
        {
            _gl.Enable(EnableCap.Blend);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            _gl.DepthMask(false);
            foreach (var batch in transparentBatches)
                DrawBatch(batch);
            _gl.DepthMask(true);
            _gl.Disable(EnableCap.Blend);
        }
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        _gl.BindVertexArray(0);
    }

    private void DrawBatch(LaboratoryMeshBatch batch)
    {
        var useTexture = batch.Texture != null;
        _gl.Uniform1(_useTextureLocation, useTexture ? 1 : 0);
        _gl.Uniform1(_transparentLocation, batch.Transparent ? 1 : 0);
        if (batch.Texture != null)
            _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.Texture]);
        _gl.DrawArrays(PrimitiveType.Triangles, batch.FirstVertex, (uint)batch.VertexCount);
    }

    private void LoadTextures(IReadOnlyList<LaboratoryCharacterTexture> characterTextures)
    {
        foreach (var name in new[] { "floor", "wall" })
        {
            var pixels = LaboratoryScene.CreateTexture(name, 128, out var width, out var height);
            var texture = _gl.GenTexture();
            _gl.BindTexture(TextureTarget.Texture2D, texture);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
            fixed (byte* data = pixels)
                _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, data);
            _textures.Add(name, texture);
        }
        foreach (var characterTexture in characterTextures)
        {
            var texture = _gl.GenTexture();
            _gl.BindTexture(TextureTarget.Texture2D, texture);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            fixed (byte* data = characterTexture.Pixels)
                _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba, (uint)characterTexture.Width, (uint)characterTexture.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, data);
            _textures.Add(characterTexture.Name, texture);
        }
        _gl.BindTexture(TextureTarget.Texture2D, 0);
    }

    private uint CreateProgram()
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
        var fragmentSource = "#version 330 core\n" + @"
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
        var vertex = CompileShader(ShaderType.VertexShader, vertexSource);
        var fragment = CompileShader(ShaderType.FragmentShader, fragmentSource);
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
            throw new InvalidOperationException($"Laboratory shader linking failed: {log}");
        }
        return program;
    }

    private uint CompileShader(ShaderType type, string source)
    {
        var shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out var compiled);
        if (compiled != 0)
            return shader;
        var log = _gl.GetShaderInfoLog(shader);
        _gl.DeleteShader(shader);
        throw new InvalidOperationException($"Laboratory {type} compilation failed: {log}");
    }

    public void Dispose()
    {
        foreach (var texture in _textures.Values)
            _gl.DeleteTexture(texture);
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteVertexArray(_vao);
        _gl.DeleteProgram(_program);
    }
}
