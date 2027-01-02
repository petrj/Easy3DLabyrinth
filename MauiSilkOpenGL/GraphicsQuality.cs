namespace MauiSilkOpenGL;

public enum GraphicsQuality
{
    Low = 0,
    Medium = 1,
    High = 2,
    Ultra = 3
}

public sealed record GraphicsQualityOption(GraphicsQuality Quality, string DisplayName, string Description);

public readonly record struct GraphicsQualitySettings(
    GraphicsQuality Quality,
    int MaxCharacterTextureSize,
    int MaxPropTextureSize,
    int RoomTextureSize,
    bool UseAreaDownsample,
    bool UseMipmaps,
    bool UseNormalMaps,
    bool UsePbrMaps,
    float MaxAnisotropy,
    int MsaaSamples,
    int ShaderQuality)
{
    public const string PreferenceKey = "GraphicsQuality";

    public static GraphicsQuality DefaultQuality =>
#if ANDROID
        GraphicsQuality.Medium;
#else
        GraphicsQuality.High;
#endif

    public static GraphicsQualityOption[] Options { get; } =
    [
        new(GraphicsQuality.Low, "Low (Fast)", "512px textures · Fast lighting"),
        new(GraphicsQuality.Medium, "Medium (Balanced)", "1024px textures · Mipmaps · 4x anisotropy"),
        new(GraphicsQuality.High, "High (Detailed)", "2048px textures · Normal/PBR maps · 8x anisotropy · 4x MSAA"),
        new(GraphicsQuality.Ultra, "Ultra (Maximum)", "4096px textures · GGX PBR + Skin SSS + Eye gloss · 16x anisotropy · 4x MSAA")
    ];

    public static GraphicsQualityOption GetOption(GraphicsQuality quality)
    {
        foreach (var option in Options)
        {
            if (option.Quality == quality)
                return option;
        }
        return Options[1];
    }

    public static GraphicsQualitySettings For(GraphicsQuality quality) => quality switch
    {
        GraphicsQuality.Low => new GraphicsQualitySettings(
            Quality: GraphicsQuality.Low,
            MaxCharacterTextureSize: 512,
            MaxPropTextureSize: 512,
            RoomTextureSize: 512,
            UseAreaDownsample: false,
            UseMipmaps: false,
            UseNormalMaps: false,
            UsePbrMaps: false,
            MaxAnisotropy: 1f,
            MsaaSamples: 0,
            ShaderQuality: 0),

        GraphicsQuality.High => new GraphicsQualitySettings(
            Quality: GraphicsQuality.High,
#if ANDROID
            MaxCharacterTextureSize: 1024,
            MaxPropTextureSize: 512,
            RoomTextureSize: 512,
#else
            MaxCharacterTextureSize: 2048,
            MaxPropTextureSize: 1024,
            RoomTextureSize: 1024,
#endif
            UseAreaDownsample: true,
            UseMipmaps: true,
            UseNormalMaps: true,
            UsePbrMaps: true,
            MaxAnisotropy: 8f,
            MsaaSamples: 4,
            ShaderQuality: 2),

        GraphicsQuality.Ultra => new GraphicsQualitySettings(
            Quality: GraphicsQuality.Ultra,
#if ANDROID
            MaxCharacterTextureSize: 1024,
            MaxPropTextureSize: 1024,
            RoomTextureSize: 1024,
#else
            MaxCharacterTextureSize: 4096,
            MaxPropTextureSize: 2048,
            RoomTextureSize: 2048,
#endif
            UseAreaDownsample: true,
            UseMipmaps: true,
            UseNormalMaps: true,
            UsePbrMaps: true,
            MaxAnisotropy: 16f,
            MsaaSamples: 4,
            ShaderQuality: 3),

        _ => new GraphicsQualitySettings(
            Quality: GraphicsQuality.Medium,
            MaxCharacterTextureSize: 1024,
            MaxPropTextureSize: 512,
            RoomTextureSize: 512,
            UseAreaDownsample: true,
            UseMipmaps: true,
            UseNormalMaps: false,
            UsePbrMaps: false,
            MaxAnisotropy: 4f,
            MsaaSamples: 0,
            ShaderQuality: 1)
    };
}
