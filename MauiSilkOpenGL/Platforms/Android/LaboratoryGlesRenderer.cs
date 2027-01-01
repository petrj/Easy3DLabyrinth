#if ANDROID
using Android.Opengl;
using Java.Nio;
using MauiSilkOpenGL.OpenGL;
using KhronosEglConfig = Javax.Microedition.Khronos.Egl.EGLConfig;
using KhronosGL10 = Javax.Microedition.Khronos.Opengles.IGL10;

namespace MauiSilkOpenGL.Platforms.Android;

internal sealed class LaboratoryGlesRenderer : Java.Lang.Object, GLSurfaceView.IRenderer
{
    private const int CullFaceCapability = 0x0B44;

    private readonly LaboratoryModel _laboratory;
    private readonly float[] _projection = new float[16];
    private readonly float[] _view = new float[16];
    private readonly float[] _viewProjection = new float[16];
    private FloatBuffer? _vertices;
    private readonly Dictionary<string, int> _textures = new(StringComparer.Ordinal);
    private readonly LaboratoryMeshBatch[] _batches;
    private readonly LaboratoryCharacterTexture[] _characterTextures;
    private int _program;
    private int _positionLocation;
    private int _textureCoordinateLocation;
    private int _colorLocation;
    private int _viewProjectionLocation;
    private int _textureLocation;
    private int _useTextureLocation;
    private int _transparentLocation;

    public LaboratoryGlesRenderer(LaboratoryModel laboratory)
    {
        _laboratory = laboratory;
        var mesh = LaboratoryScene.CreateMesh();
        _batches = mesh.Batches;
        _characterTextures = mesh.CharacterTextures;
        var buffer = ByteBuffer.AllocateDirect(mesh.Vertices.Length * sizeof(float));
        buffer.Order(ByteOrder.NativeOrder());
        _vertices = buffer.AsFloatBuffer();
        _vertices.Put(mesh.Vertices);
        _vertices.Position(0);
    }

    public void OnSurfaceCreated(KhronosGL10? gl, KhronosEglConfig? config)
    {
        GLES20.GlEnable(GLES20.GlDepthTest);
        GLES20.GlDisable(CullFaceCapability);
        GLES20.GlClearColor(0.018f, 0.028f, 0.045f, 1f);
        var vertex = LoadShader(GLES20.GlVertexShader, @"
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
}");
        var fragment = LoadShader(GLES20.GlFragmentShader, @"
precision mediump float;
uniform sampler2D uTexture;
uniform bool uUseTexture;
uniform bool uTransparent;
varying vec2 vTexCoord;
varying vec3 vColor;
void main() {
    vec4 texel = uUseTexture ? texture2D(uTexture, vTexCoord) : vec4(1.0);
    gl_FragColor = vec4(vColor * texel.rgb, uTransparent ? texel.a : 1.0);
}");
        _program = GLES20.GlCreateProgram();
        GLES20.GlAttachShader(_program, vertex);
        GLES20.GlAttachShader(_program, fragment);
        GLES20.GlLinkProgram(_program);
        GLES20.GlDeleteShader(vertex);
        GLES20.GlDeleteShader(fragment);
        var linked = new int[1];
        GLES20.GlGetProgramiv(_program, GLES20.GlLinkStatus, linked, 0);
        if (linked[0] == 0)
        {
            var log = GLES20.GlGetProgramInfoLog(_program);
            GLES20.GlDeleteProgram(_program);
            throw new InvalidOperationException($"Laboratory OpenGL ES shader linking failed: {log}");
        }
        _positionLocation = GLES20.GlGetAttribLocation(_program, "aPosition");
        _textureCoordinateLocation = GLES20.GlGetAttribLocation(_program, "aTexCoord");
        _colorLocation = GLES20.GlGetAttribLocation(_program, "aColor");
        _viewProjectionLocation = GLES20.GlGetUniformLocation(_program, "uViewProjection");
        _textureLocation = GLES20.GlGetUniformLocation(_program, "uTexture");
        _useTextureLocation = GLES20.GlGetUniformLocation(_program, "uUseTexture");
        _transparentLocation = GLES20.GlGetUniformLocation(_program, "uTransparent");
        LoadTextures();
    }

    public void OnSurfaceChanged(KhronosGL10? gl, int width, int height)
    {
        GLES20.GlViewport(0, 0, width, height);
        Matrix.PerspectiveM(_projection, 0, 45f, (float)width / Math.Max(height, 1), 0.1f, 100f);
    }

    public void OnDrawFrame(KhronosGL10? gl)
    {
        GLES20.GlDisable(CullFaceCapability);
        GLES20.GlClear(GLES20.GlColorBufferBit | GLES20.GlDepthBufferBit);
        var snapshot = _laboratory.CreateSnapshot();
        var yaw = snapshot.Yaw * (MathF.PI / 180f);
        var pitch = snapshot.Pitch * (MathF.PI / 180f);
        var cosPitch = MathF.Cos(pitch);
        var eyeX = snapshot.Position.X;
        var eyeY = LaboratoryScene.PlayerEyeHeight;
        var eyeZ = snapshot.Position.Y;
        Matrix.SetLookAtM(_view, 0, eyeX, eyeY, eyeZ,
            eyeX + MathF.Sin(yaw) * cosPitch, eyeY + MathF.Sin(pitch), eyeZ + MathF.Cos(yaw) * cosPitch, 0, 1, 0);
        Matrix.MultiplyMM(_viewProjection, 0, _projection, 0, _view, 0);

        GLES20.GlUseProgram(_program);
        GLES20.GlUniformMatrix4fv(_viewProjectionLocation, 1, false, _viewProjection, 0);
        GLES20.GlUniform1i(_textureLocation, 0);
        if (_vertices == null)
            return;

        const int stride = 8 * sizeof(float);
        _vertices.Position(0);
        GLES20.GlEnableVertexAttribArray(_positionLocation);
        GLES20.GlVertexAttribPointer(_positionLocation, 3, GLES20.GlFloat, false, stride, _vertices);
        _vertices.Position(3);
        GLES20.GlEnableVertexAttribArray(_textureCoordinateLocation);
        GLES20.GlVertexAttribPointer(_textureCoordinateLocation, 2, GLES20.GlFloat, false, stride, _vertices);
        _vertices.Position(5);
        GLES20.GlEnableVertexAttribArray(_colorLocation);
        GLES20.GlVertexAttribPointer(_colorLocation, 3, GLES20.GlFloat, false, stride, _vertices);
        GLES20.GlActiveTexture(GLES20.GlTexture0);
        foreach (var batch in _batches.Where(batch => !batch.Transparent))
            DrawBatch(batch);

        var transparentBatches = _batches.Where(batch => batch.Transparent).ToArray();
        if (transparentBatches.Length > 0)
        {
            GLES20.GlEnable(GLES20.GlBlend);
            GLES20.GlBlendFunc(GLES20.GlSrcAlpha, GLES20.GlOneMinusSrcAlpha);
            GLES20.GlDepthMask(false);
            foreach (var batch in transparentBatches)
                DrawBatch(batch);
            GLES20.GlDepthMask(true);
            GLES20.GlDisable(GLES20.GlBlend);
        }
        GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
        GLES20.GlDisableVertexAttribArray(_positionLocation);
        GLES20.GlDisableVertexAttribArray(_textureCoordinateLocation);
        GLES20.GlDisableVertexAttribArray(_colorLocation);
    }

    private void DrawBatch(LaboratoryMeshBatch batch)
    {
        var useTexture = batch.Texture != null;
        GLES20.GlUniform1i(_useTextureLocation, useTexture ? 1 : 0);
        GLES20.GlUniform1i(_transparentLocation, batch.Transparent ? 1 : 0);
        if (batch.Texture != null)
            GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.Texture]);
        GLES20.GlDrawArrays(GLES20.GlTriangles, batch.FirstVertex, batch.VertexCount);
    }

    private void LoadTextures()
    {
        _textures.Clear();
        foreach (var name in new[] { "floor", "wall" })
        {
            var pixels = LaboratoryScene.CreateTexture(name, 128, out var width, out var height);
            var pixelBuffer = ByteBuffer.AllocateDirect(pixels.Length);
            pixelBuffer.Put(pixels);
            pixelBuffer.Position(0);
            var ids = new int[1];
            GLES20.GlGenTextures(1, ids, 0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, ids[0]);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlRepeat);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlRepeat);
            GLES20.GlTexImage2D(GLES20.GlTexture2d, 0, GLES20.GlRgba, width, height, 0, GLES20.GlRgba, GLES20.GlUnsignedByte, pixelBuffer);
            _textures.Add(name, ids[0]);
        }
        foreach (var characterTexture in _characterTextures)
        {
            var pixelBuffer = ByteBuffer.AllocateDirect(characterTexture.Pixels.Length);
            pixelBuffer.Put(characterTexture.Pixels);
            pixelBuffer.Position(0);
            var ids = new int[1];
            GLES20.GlGenTextures(1, ids, 0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, ids[0]);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlTexImage2D(GLES20.GlTexture2d, 0, GLES20.GlRgba, characterTexture.Width, characterTexture.Height, 0,
                GLES20.GlRgba, GLES20.GlUnsignedByte, pixelBuffer);
            _textures.Add(characterTexture.Name, ids[0]);
        }
        GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
    }

    private static int LoadShader(int type, string source)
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
        throw new InvalidOperationException($"Laboratory OpenGL ES shader compilation failed: {log}");
    }
}
#endif
