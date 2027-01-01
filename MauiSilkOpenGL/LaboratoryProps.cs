using System.Numerics;

namespace MauiSilkOpenGL;

internal sealed record LaboratoryPropInstance(
    LaboratorySkinnedModel Model,
    Matrix4x4 WorldTransform);

internal static class LaboratoryProps
{
    private const string PropsDirectory = "LabProps";
    private const float DegreesToRadians = MathF.PI / 180f;

    public static readonly (Vector3 SeatPosition, float FacingYawDegrees)[] PcDeskSeats =
    [
        (new Vector3(-5.24f, 0f, -2.53f), 180f),
        (new Vector3(-0.04f, 0f, -2.53f), 180f),
        (new Vector3(5.16f, 0f, -2.53f), 180f)
    ];

    public static readonly (Vector3 SeatPosition, float FacingYawDegrees) BossSeat =
        (new Vector3(15.96f, 0f, 5.14f), 180f);

    private static readonly Dictionary<string, (Vector3 Position, float YawDegrees)[]> CuratedLayouts =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["lab_workstation.glb"] =
            [
                (new Vector3(-7f, 0f, -10.6f), 0f),
                (new Vector3(0f, 0f, -10.6f), 0f),
                (new Vector3(7f, 0f, -10.6f), 0f)
            ],
            ["lab_desk_pc.glb"] =
            [
                (new Vector3(-5.2f, 0f, -3.2f), 0f),
                (new Vector3(0f, 0f, -3.2f), 0f),
                (new Vector3(5.2f, 0f, -3.2f), 0f),
                // Executive PC desk inside the Boss's Office
                (new Vector3(16.50f, 0f, 4.10f), 0f)
            ],
            ["lab_chair.glb"] =
            [
                (new Vector3(-5.24f, 0f, -2.44f), 180f),
                (new Vector3(-0.04f, 0f, -2.44f), 180f),
                (new Vector3(5.16f, 0f, -2.44f), 180f),
                // Boss's swivel chair behind the desk + visitor chair in front
                (new Vector3(15.96f, 0f, 5.18f), 180f),
                (new Vector3(15.65f, 0f, 2.75f), 25f)
            ],
            ["lab_exam_table.glb"] =
            [
                (new Vector3(-9.1f, 0f, 1.5f), 0f),
                (new Vector3(9.1f, 0f, 1.5f), 180f)
            ],
            ["lab_cabinet.glb"] =
            [
                (new Vector3(-9.1f, 0f, -1.1f), 0f),
                (new Vector3(9.1f, 0f, -1.1f), 0f),
                // Executive storage cabinets along the back wall of the Boss's Office
                (new Vector3(19.15f, 0f, 2.55f), -90f),
                (new Vector3(19.15f, 0f, 7.25f), -90f)
            ],
            ["lab_bio_pod.glb"] =
            [
                (new Vector3(-9.4f, 0f, -7.2f), 25f),
                (new Vector3(9.4f, 0f, -7.2f), -25f)
            ],
            ["lab_server_rack.glb"] =
            [
                (new Vector3(-11.2f, 0f, -5.2f), 90f),
                (new Vector3(11.2f, 0f, -5.2f), -90f)
            ],
            ["lab_crate.glb"] =
            [
                (new Vector3(-9.6f, 0f, 7.6f), 18f),
                (new Vector3(9.6f, 0f, 7.6f), -24f)
            ]
        };

    // Open perimeter slots for any additional custom .glb props dropped into Resources/Raw/LabProps/.
    private static readonly (Vector3 Position, float YawDegrees)[] CustomPropSlots =
    [
        (new Vector3(-6.2f, 0f, 8.2f), 165f),
        (new Vector3(6.2f, 0f, 8.2f), -165f),
        (new Vector3(-9.4f, 0f, 4.8f), 90f),
        (new Vector3(9.4f, 0f, 4.8f), -90f),
        (new Vector3(-3.6f, 0f, 9.2f), 180f),
        (new Vector3(3.6f, 0f, 9.2f), 180f),
        (new Vector3(-3.5f, 0f, -7.2f), 0f),
        (new Vector3(3.5f, 0f, -7.2f), 0f)
    ];

    public static (LaboratoryPropInstance[] Instances, LaboratoryCharacterTexture[] Textures) LoadAll()
    {
        var assetPaths = LaboratoryCharacterModel.DiscoverGlbAssetPaths(PropsDirectory);
        if (assetPaths.Length == 0)
            return ([], []);

        var instances = new List<LaboratoryPropInstance>();
        var textures = new List<LaboratoryCharacterTexture>();
        var customSlotIndex = 0;

        for (var i = 0; i < assetPaths.Length; i++)
        {
            var assetPath = assetPaths[i];
            var fileName = Path.GetFileName(assetPath);
            var model = LaboratoryCharacterModel.LoadSkinnedProp(
                assetPath,
                $"prop_{i}",
                fallbackExtent: 1.5f,
                minRealisticExtent: 0.10f,
                maxRealisticExtent: 6.0f);
            textures.AddRange(model.Textures);

            if (CuratedLayouts.TryGetValue(fileName, out var placements))
            {
                foreach (var (position, yawDegrees) in placements)
                {
                    var world = Matrix4x4.CreateRotationY(yawDegrees * DegreesToRadians)
                              * Matrix4x4.CreateTranslation(position);
                    instances.Add(new LaboratoryPropInstance(model, world));
                }
            }
            else
            {
                var (position, yawDegrees) = customSlotIndex < CustomPropSlots.Length
                    ? CustomPropSlots[customSlotIndex]
                    : (new Vector3(-7.5f + (customSlotIndex % 6) * 3.0f, 0f, 6.2f), 180f);
                customSlotIndex++;
                var world = Matrix4x4.CreateRotationY(yawDegrees * DegreesToRadians)
                          * Matrix4x4.CreateTranslation(position);
                instances.Add(new LaboratoryPropInstance(model, world));
            }
        }

        return (instances.ToArray(), textures.ToArray());
    }
}
