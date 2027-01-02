namespace MauiSilkOpenGL;

public enum GraphicsQuality
{
    Low = 0,
    Medium = 1,
    High = 2
}

public sealed record GraphicsQualityOption(GraphicsQuality Quality, string DisplayName);

public readonly record struct GraphicsQualitySettings(
    GraphicsQuality Quality,
    int MaxCharacterTextureSize,
    int MaxPropTextureSize,
    int RoomTextureSize,
    bool UseAreaDownsample,
    bool UseMipmaps,
    bool UseNormalMaps,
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
        new(GraphicsQuality.Low, "Low (Fast)"),
        new(GraphicsQuality.Medium, "Medium (Balanced)"),
        new(GraphicsQuality.High, "High (Detailed)")
    ];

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
            ShaderQuality: 0),

        GraphicsQuality.High => new GraphicsQualitySettings(
            Quality: GraphicsQuality.High,
            MaxCharacterTextureSize: 2048,
            MaxPropTextureSize: 1024,
            RoomTextureSize: 1024,
            UseAreaDownsample: true,
            UseMipmaps: true,
            UseNormalMaps: true,
            ShaderQuality: 2),

        _ => new GraphicsQualitySettings(
            Quality: GraphicsQuality.Medium,
            MaxCharacterTextureSize: 1024,
            MaxPropTextureSize: 512,
            RoomTextureSize: 512,
            UseAreaDownsample: true,
            UseMipmaps: true,
            UseNormalMaps: false,
            ShaderQuality: 1)
    };
}
