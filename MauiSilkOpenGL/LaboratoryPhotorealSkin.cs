using System.Numerics;
using StbImageSharp;

namespace MauiSilkOpenGL;

/// <summary>
/// Memory-lean runtime photorealistic skin projector for selected laboratory characters.
/// Never modifies any .glb asset on disk: streams synthetic studio source photos one body region
/// at a time from Resources/Raw/SkinPacks/, splits the MakeHuman body mesh at runtime into
/// dedicated UDIM-style sub-meshes (Head, Hands, Feet, Body), projects directly inside the
/// triangle rasterizer (zero intermediate 3D position/normal maps), adapts skin tone to match
/// each character's natural complexion, and synthesizes compact Normal, Roughness, and AO maps.
/// </summary>
internal static class LaboratoryPhotorealSkin
{
    private const string PackDirectory = "SkinPacks";

    private const byte MetaValid = 1;
    private const byte MetaTZone = 2;
    private const byte MetaLip = 4;
    private const byte MetaDorsal = 8;
    private const byte MetaPalmSole = 16;

    internal enum SkinProfile
    {
        Male,
        Female
    }

    private enum BodyRegion : byte
    {
        Body = 0,
        Head = 1,
        Hands = 2,
        Feet = 3
    }

    private readonly record struct OrthoCamera(
        Vector3 Origin,
        Vector3 AxisU,
        Vector3 AxisV,
        Vector3 AxisD,
        float HalfExtent);

    private sealed record PreparedPhoto(
        int Width,
        int Height,
        byte[] Rgb,
        byte[] FgAlpha,
        Vector3 MedianSkinRgb,
        float TopFrac = 0.061f);

    public static SkinProfile? TryGetProfile(string assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
            return null;

        var name = Path.GetFileNameWithoutExtension(assetPath);
        if (name.StartsWith("fighter", StringComparison.OrdinalIgnoreCase))
            return SkinProfile.Male;

        if (name.StartsWith("woman", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("office_female", StringComparison.OrdinalIgnoreCase))
            return SkinProfile.Female;

        return null;
    }

    public static void TryApply(
        string assetPath,
        string texturePrefix,
        float modelScale,
        List<LaboratoryCharacterModel.SkinnedPrimitiveRaw> rawPrimitives,
        ref LaboratoryCharacterTexture[] textures,
        GraphicsQualitySettings quality)
    {
        var profile = TryGetProfile(assetPath);
        if (!profile.HasValue || rawPrimitives.Count == 0)
            return;

        var bodyIndex = FindPrimaryBodyPrimitiveIndex(rawPrimitives);
        if (bodyIndex < 0)
            return;

        var bodyPrimitive = rawPrimitives[bodyIndex];
        if (string.IsNullOrEmpty(bodyPrimitive.Texture) || bodyPrimitive.Indices.Length < 9)
            return;

        var baseTexIndex = Array.FindIndex(
            textures,
            t => string.Equals(t.Name, bodyPrimitive.Texture, StringComparison.Ordinal));
        if (baseTexIndex < 0)
            return;

        // 1. Classify connected UV islands of the MakeHuman body mesh (zero partial triangles).
        var (bodyTris, headTris, handTris, footTris) = SplitByUvIslands(bodyPrimitive);
        if (headTris.Count == 0 && handTris.Count == 0 && footTris.Count == 0)
            return;

        var prefix = profile.Value == SkinProfile.Male ? "male" : "female";
        var baseTex = textures[baseTexIndex];
        var targetBodySkin = SampleTorsoSkinColor(baseTex);
        var refFaceSkin = new Vector3(218f, 158f, 126f);
        ComputeToneScale(targetBodySkin, refFaceSkin, out var toneScale, out var isDarkSkin);

        var textureList = new List<LaboratoryCharacterTexture>(textures);
        var addedPrimitives = new List<LaboratoryCharacterModel.SkinnedPrimitiveRaw>(3);
        var bodyTopY = FindMaxY(bodyPrimitive.Positions);

        // 2. HEAD / FACE (streamed: load face photo -> project -> immediately release photo memory).
        if (headTris.Count > 0)
        {
            var facePhoto = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_face.jpg", isFace: true);
            if (facePhoto != null)
            {
                refFaceSkin = facePhoto.MedianSkinRgb;
                ComputeToneScale(targetBodySkin, refFaceSkin, out toneScale, out isDarkSkin);

                var headSub = BuildRemappedSubPrimitive(bodyPrimitive, headTris);
                var faceCam = ComputeFaceCamera(headSub.Positions, modelScale, facePhoto.TopFrac);
                var (tileW, tileH) = ChooseHeadTileSize(facePhoto, quality);

                var albedo = RasterizeAndProjectSingleView(
                    headSub,
                    facePhoto,
                    faceCam,
                    tileW,
                    tileH,
                    toneScale,
                    refFaceSkin,
                    bodyTopY,
                    out var meta);

                if (!quality.UseNormalMaps)
                    EnhanceAlbedoMicroClarity(albedo, meta, tileW, tileH, strength: 0.22f);

                addedPrimitives.Add(CreateRegionPrimitive(
                    headSub,
                    $"{texturePrefix}:photoreal_head",
                    albedo,
                    meta,
                    tileW,
                    tileH,
                    BodyRegion.Head,
                    profile.Value,
                    quality,
                    textureList));

                // Seamlessly project lower neck/collarbone onto the remaining Body V-collar.
                if (bodyTris.Count > 0)
                {
                    var patchedBody = PatchBodyCollarFromFace(
                        baseTex,
                        bodyPrimitive,
                        bodyTris,
                        facePhoto,
                        faceCam,
                        toneScale);
#if ANDROID
                    // Head, hands, and feet now have their own dedicated high-res tiles; compact the
                    // mostly-covered torso texture to 512x512 on Android to save ~3-15 MB per character.
                    if (patchedBody.Width > 512 || patchedBody.Height > 512)
                        patchedBody = DownsampleRgbaTexture(patchedBody, 512, 512);
#endif
                    textureList[baseTexIndex] = patchedBody;
                }
            }
        }

        // 3. HANDS (streamed: load dorsal + palm -> project -> immediately release both).
        if (handTris.Count > 0)
        {
            var handDorsal = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_hand_dorsal.jpg", isFace: false);
            var handPalm = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_hand_palm.jpg", isFace: false);
            if (handDorsal != null || handPalm != null)
            {
                var handSub = BuildRemappedSubPrimitive(bodyPrimitive, handTris);
                var (dorsalCam, palmCam) = ComputeHandCameras(handSub.Positions, bodyTopY, modelScale);
                var maxSrc = Math.Max(handDorsal?.Width ?? 0, handPalm?.Width ?? 0);
                var (tileW, tileH) = ChoosePairTileSize(maxSrc, quality);

                var dorsalTone = ComputeHarmonizedTone(targetBodySkin, handDorsal?.MedianSkinRgb ?? refFaceSkin, isDarkSkin, 0.78f);
                var palmTone = ComputeHarmonizedTone(targetBodySkin, handPalm?.MedianSkinRgb ?? refFaceSkin, isDarkSkin, 0.72f);

                var albedo = RasterizeAndProjectDualView(
                    handSub,
                    handDorsal,
                    dorsalCam,
                    dorsalTone,
                    handPalm,
                    palmCam,
                    palmTone,
                    tileW,
                    tileH,
                    isDarkSkin,
                    refFaceSkin,
                    out var meta);

                if (!quality.UseNormalMaps)
                    EnhanceAlbedoMicroClarity(albedo, meta, tileW, tileH, strength: 0.30f);

                addedPrimitives.Add(CreateRegionPrimitive(
                    handSub,
                    $"{texturePrefix}:photoreal_hands",
                    albedo,
                    meta,
                    tileW,
                    tileH,
                    BodyRegion.Hands,
                    profile.Value,
                    quality,
                    textureList));
            }
        }

        // 4. FEET (streamed: load top + sole -> project -> immediately release both).
        if (footTris.Count > 0)
        {
            var footTop = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_foot_top.jpg", isFace: false);
            var footSole = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_foot_sole.jpg", isFace: false);
            if (footTop != null || footSole != null)
            {
                var footSub = BuildRemappedSubPrimitive(bodyPrimitive, footTris);
                var (topCam, soleCam) = ComputeFootCameras(footSub.Positions, modelScale, profile.Value);
                var maxSrc = Math.Max(footTop?.Width ?? 0, footSole?.Width ?? 0);
                var (tileW, tileH) = ChoosePairTileSize(maxSrc, quality);

                var topTone = ComputeHarmonizedTone(targetBodySkin, footTop?.MedianSkinRgb ?? refFaceSkin, isDarkSkin, 0.80f);
                var soleTone = ComputeHarmonizedTone(targetBodySkin, footSole?.MedianSkinRgb ?? refFaceSkin, isDarkSkin, 0.72f);

                var albedo = RasterizeAndProjectDualView(
                    footSub,
                    footTop,
                    topCam,
                    topTone,
                    footSole,
                    soleCam,
                    soleTone,
                    tileW,
                    tileH,
                    isDarkSkin,
                    refFaceSkin,
                    out var meta);

                if (!quality.UseNormalMaps)
                    EnhanceAlbedoMicroClarity(albedo, meta, tileW, tileH, strength: 0.30f);

                addedPrimitives.Add(CreateRegionPrimitive(
                    footSub,
                    $"{texturePrefix}:photoreal_feet",
                    albedo,
                    meta,
                    tileW,
                    tileH,
                    BodyRegion.Feet,
                    profile.Value,
                    quality,
                    textureList));
            }
        }

        if (addedPrimitives.Count == 0)
            return;

        if (bodyTris.Count > 0)
        {
            rawPrimitives[bodyIndex] = bodyPrimitive with
            {
                Indices = bodyTris.ToArray(),
                SurfaceKind = LaboratorySurfaceKind.Skin
            };
            rawPrimitives.AddRange(addedPrimitives);
        }
        else
        {
            rawPrimitives[bodyIndex] = addedPrimitives[0];
            for (var i = 1; i < addedPrimitives.Count; i++)
                rawPrimitives.Add(addedPrimitives[i]);
        }

        textures = textureList.ToArray();
    }

    private static (int Width, int Height) ChooseHeadTileSize(PreparedPhoto facePhoto, GraphicsQualitySettings q)
    {
        var maxSrc = Math.Max(facePhoto.Width, facePhoto.Height);
#if ANDROID
        // Dedicated Head tile at 1024x1024 already yields ~4x higher face texel density than a 2048 full-body atlas,
        // and 1024x2048 on Ultra matches the 1:2 MakeHuman head aspect ratio while staying safely inside Android RAM/VRAM.
        return q.Quality switch
        {
            GraphicsQuality.Low => (512, 512),
            GraphicsQuality.Medium => (1024, 1024),
            GraphicsQuality.High => (1024, 1024),
            GraphicsQuality.Ultra => (1024, 2048),
            _ => (1024, 1024)
        };
#else
        return q.Quality switch
        {
            GraphicsQuality.Low => (512, 512),
            GraphicsQuality.Medium => (1024, 1024),
            GraphicsQuality.High => maxSrc > 1024 ? (2048, 2048) : (1024, 2048),
            GraphicsQuality.Ultra => maxSrc > 2048 ? (4096, 4096) : (2048, 2048),
            _ => (1024, 1024)
        };
#endif
    }

    private static (int Width, int Height) ChoosePairTileSize(int maxSrcDim, GraphicsQualitySettings q)
    {
        // Left + right hand or foot UV islands have ~2:1 aspect ratio, so 2:1 power-of-two tiles give square texels.
        // Even on Low (Fast), 1024x512 (512x512 per hand/foot, only 2 MB) keeps fingernails, knuckles, and toes sharp!
#if ANDROID
        return q.Quality switch
        {
            GraphicsQuality.Low => (1024, 512),
            GraphicsQuality.Medium => (1024, 512),
            GraphicsQuality.High => (1024, 512),
            GraphicsQuality.Ultra => (1024, 512),
            _ => (1024, 512)
        };
#else
        return q.Quality switch
        {
            GraphicsQuality.Low => (1024, 512),
            GraphicsQuality.Medium => (1024, 512),
            GraphicsQuality.High => (2048, 1024),
            GraphicsQuality.Ultra => maxSrcDim > 1536 ? (4096, 2048) : (2048, 1024),
            _ => (1024, 512)
        };
#endif
    }

    private static int FindPrimaryBodyPrimitiveIndex(List<LaboratoryCharacterModel.SkinnedPrimitiveRaw> primitives)
    {
        for (var i = 0; i < primitives.Count; i++)
        {
            if (!primitives[i].Transparent && primitives[i].SurfaceKind == LaboratorySurfaceKind.Skin)
                return i;
        }
        for (var i = 0; i < primitives.Count; i++)
        {
            if (!primitives[i].Transparent && !string.IsNullOrEmpty(primitives[i].Texture))
                return i;
        }
        return -1;
    }

    private static (List<uint> Body, List<uint> Head, List<uint> Hands, List<uint> Feet) SplitByUvIslands(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw primitive)
    {
        var vertCount = primitive.Positions.Length;
        var indices = primitive.Indices;
        var uvs = primitive.TextureCoordinates;

        var parent = new int[vertCount];
        for (var i = 0; i < vertCount; i++)
            parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
                parent[ra] = rb;
        }

        for (var i = 0; i < indices.Length; i += 3)
        {
            Union((int)indices[i], (int)indices[i + 1]);
            Union((int)indices[i + 1], (int)indices[i + 2]);
        }

        var bounds = new Dictionary<int, (float UMin, float UMax, float VMin, float VMax, int TriCount)>();
        for (var i = 0; i < indices.Length; i += 3)
        {
            var r = Find((int)indices[i]);
            if (!bounds.TryGetValue(r, out var b))
                b = (float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity, float.NegativeInfinity, 0);

            for (var k = 0; k < 3; k++)
            {
                var uv = uvs[indices[i + k]];
                if (uv.X < b.UMin) b.UMin = uv.X;
                if (uv.X > b.UMax) b.UMax = uv.X;
                if (uv.Y < b.VMin) b.VMin = uv.Y;
                if (uv.Y > b.VMax) b.VMax = uv.Y;
            }
            b.TriCount++;
            bounds[r] = b;
        }

        var rootRegion = new Dictionary<int, BodyRegion>(bounds.Count);
        foreach (var (root, b) in bounds)
        {
            if (b.TriCount >= 400 && b.UMin > 0.60f && b.VMin > 0.12f && b.VMax < 0.86f)
                rootRegion[root] = BodyRegion.Head;
            else if (b.TriCount >= 400 && b.UMin > 0.34f && b.UMax < 0.78f && b.VMax < 0.22f)
                rootRegion[root] = BodyRegion.Hands;
            else if (b.TriCount >= 400 && b.UMax < 0.38f && b.VMax < 0.20f)
                rootRegion[root] = BodyRegion.Feet;
            else
                rootRegion[root] = BodyRegion.Body;
        }

        var bodyTris = new List<uint>(indices.Length / 2);
        var headTris = new List<uint>(indices.Length / 3);
        var handTris = new List<uint>(indices.Length / 3);
        var footTris = new List<uint>(indices.Length / 4);

        for (var i = 0; i < indices.Length; i += 3)
        {
            var r = Find((int)indices[i]);
            var dst = rootRegion[r] switch
            {
                BodyRegion.Head => headTris,
                BodyRegion.Hands => handTris,
                BodyRegion.Feet => footTris,
                _ => bodyTris
            };
            dst.Add(indices[i]);
            dst.Add(indices[i + 1]);
            dst.Add(indices[i + 2]);
        }

        return (bodyTris, headTris, handTris, footTris);
    }

    private static LaboratoryCharacterModel.SkinnedPrimitiveRaw BuildRemappedSubPrimitive(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw src,
        List<uint> triIndices)
    {
        var remap = new Dictionary<uint, uint>(triIndices.Count / 2);
        var newIndices = new uint[triIndices.Count];
        var oldVertList = new List<uint>(triIndices.Count / 2);

        float minU = float.PositiveInfinity, maxU = float.NegativeInfinity;
        float minV = float.PositiveInfinity, maxV = float.NegativeInfinity;

        for (var i = 0; i < triIndices.Count; i++)
        {
            var oldIdx = triIndices[i];
            if (!remap.TryGetValue(oldIdx, out var newIdx))
            {
                newIdx = (uint)oldVertList.Count;
                remap[oldIdx] = newIdx;
                oldVertList.Add(oldIdx);

                var uv = src.TextureCoordinates[oldIdx];
                if (uv.X < minU) minU = uv.X;
                if (uv.X > maxU) maxU = uv.X;
                if (uv.Y < minV) minV = uv.Y;
                if (uv.Y > maxV) maxV = uv.Y;
            }
            newIndices[i] = newIdx;
        }

        const float pad = 0.025f;
        var invU = (1f - 2f * pad) / MathF.Max(maxU - minU, 1e-5f);
        var invV = (1f - 2f * pad) / MathF.Max(maxV - minV, 1e-5f);

        var n = oldVertList.Count;
        var positions = new Vector3[n];
        var normals = new Vector3[n];
        var texCoords = new Vector2[n];
        var joints = new Vector4[n];
        var weights = new Vector4[n];

        for (var i = 0; i < n; i++)
        {
            var o = oldVertList[i];
            positions[i] = src.Positions[o];
            normals[i] = src.Normals[o];
            var uv = src.TextureCoordinates[o];
            texCoords[i] = new Vector2(pad + (uv.X - minU) * invU, pad + (uv.Y - minV) * invV);
            joints[i] = src.Joints[o];
            weights[i] = src.Weights[o];
        }

        return src with
        {
            Positions = positions,
            Normals = normals,
            TextureCoordinates = texCoords,
            Joints = joints,
            Weights = weights,
            Indices = newIndices,
            SurfaceKind = LaboratorySurfaceKind.Skin
        };
    }

    private static OrthoCamera ComputeFaceCamera(Vector3[] headPositions, float scale, float topFrac)
    {
        var maxY = FindMaxY(headPositions);
        var headCutY = maxY - 0.30f * scale;
        float hy0 = float.PositiveInfinity, hy1 = float.NegativeInfinity;
        for (var i = 0; i < headPositions.Length; i++)
        {
            var y = headPositions[i].Y;
            if (y >= headCutY)
            {
                if (y < hy0) hy0 = y;
                if (y > hy1) hy1 = y;
            }
        }
        if (!float.IsFinite(hy0))
        {
            hy0 = maxY - 0.30f * scale;
            hy1 = maxY;
        }

        // Align the top of the 3D skull (hy1) with the top of the head in the face photo (topFrac),
        // because face photos include the neck/collarbone at the bottom so the head sits in the upper ~70%.
        var halfExtent = 0.165f * scale;
        var originY = hy1 - (0.5f - topFrac) * (2f * halfExtent);
        var origin = new Vector3(0f, originY, 0f);
        return new OrthoCamera(origin, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, halfExtent);
    }

    private static (OrthoCamera Dorsal, OrthoCamera Palm) ComputeHandCameras(Vector3[] handPositions, float bodyTopY, float scale)
    {
        var xCut = 0.25f * scale;
        var sum = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < handPositions.Length; i++)
        {
            if (handPositions[i].X > xCut)
            {
                sum += handPositions[i];
                count++;
            }
        }
        if (count < 8)
            return (
                new OrthoCamera(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.12f * scale),
                new OrthoCamera(Vector3.Zero, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ, 0.12f * scale));

        var center = sum / count;
        double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
        for (var i = 0; i < handPositions.Length; i++)
        {
            if (handPositions[i].X <= xCut) continue;
            var d = handPositions[i] - center;
            cxx += d.X * d.X; cxy += d.X * d.Y; cxz += d.X * d.Z;
            cyy += d.Y * d.Y; cyz += d.Y * d.Z; czz += d.Z * d.Z;
        }

        JacobiEigen3x3(cxx, cxy, cxz, cyy, cyz, czz, out var axisD, out _, out var axisV);

        var shoulder = new Vector3(0.20f * scale, bodyTopY - 0.39f * scale, 0f);
        if (Vector3.Dot(axisV, center - shoulder) < 0f)
            axisV = -axisV;
        if (axisD.Y < 0f)
            axisD = -axisD;

        var axisU = Vector3.Normalize(Vector3.Cross(axisV, axisD));
        axisV = Vector3.Normalize(Vector3.Cross(axisD, axisU));

        float uMin = float.PositiveInfinity, uMax = float.NegativeInfinity;
        float vMin = float.PositiveInfinity, vMax = float.NegativeInfinity;
        for (var i = 0; i < handPositions.Length; i++)
        {
            if (handPositions[i].X <= xCut) continue;
            var d = handPositions[i] - center;
            var pu = Vector3.Dot(d, axisU);
            var pv = Vector3.Dot(d, axisV);
            if (pu < uMin) uMin = pu;
            if (pu > uMax) uMax = pu;
            if (pv < vMin) vMin = pv;
            if (pv > vMax) vMax = pv;
        }

        var origin = center + axisU * ((uMin + uMax) * 0.5f) + axisV * ((vMin + vMax) * 0.5f - 0.015f * scale);
        var half = MathF.Max((uMax - uMin) * 0.5f, (vMax - vMin) * 0.5f + 0.015f * scale) * 1.18f;

        return (
            new OrthoCamera(origin, axisU, axisV, axisD, half),
            new OrthoCamera(origin, -axisU, axisV, -axisD, half));
    }

    private static (OrthoCamera Top, OrthoCamera Sole) ComputeFootCameras(Vector3[] footPositions, float scale, SkinProfile profile)
    {
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        for (var i = 0; i < footPositions.Length; i++)
        {
            var p = footPositions[i];
            if (p.X <= 0f) continue;
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;
        }

        var origin = new Vector3((minX + maxX) * 0.5f, 0.05f * scale, (minZ + maxZ) * 0.5f);
        var half = (profile == SkinProfile.Male ? 0.145f : 0.135f) * scale;
        return (
            new OrthoCamera(origin, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY, half),
            new OrthoCamera(origin, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY, half));
    }

    private static void JacobiEigen3x3(
        double a00, double a01, double a02, double a11, double a12, double a22,
        out Vector3 minVec, out Vector3 midVec, out Vector3 maxVec)
    {
        var a = new double[3, 3] { { a00, a01, a02 }, { a01, a11, a12 }, { a02, a12, a22 } };
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

        for (var iter = 0; iter < 15; iter++)
        {
            int p = 0, q = 1;
            var maxOff = Math.Abs(a[0, 1]);
            if (Math.Abs(a[0, 2]) > maxOff) { maxOff = Math.Abs(a[0, 2]); p = 0; q = 2; }
            if (Math.Abs(a[1, 2]) > maxOff) { maxOff = Math.Abs(a[1, 2]); p = 1; q = 2; }
            if (maxOff < 1e-12) break;

            var tau = (a[q, q] - a[p, p]) / (2.0 * a[p, q]);
            var t = tau >= 0 ? 1.0 / (tau + Math.Sqrt(1.0 + tau * tau)) : -1.0 / (-tau + Math.Sqrt(1.0 + tau * tau));
            var c = 1.0 / Math.Sqrt(1.0 + t * t);
            var s = t * c;

            var app = a[p, p]; var aqq = a[q, q]; var apq = a[p, q];
            a[p, p] = app - t * apq;
            a[q, q] = aqq + t * apq;
            a[p, q] = a[q, p] = 0.0;

            for (var r = 0; r < 3; r++)
            {
                if (r == p || r == q) continue;
                var arp = a[r, p]; var arq = a[r, q];
                a[r, p] = a[p, r] = c * arp - s * arq;
                a[r, q] = a[q, r] = s * arp + c * arq;
            }
            for (var r = 0; r < 3; r++)
            {
                var vrp = v[r, p]; var vrq = v[r, q];
                v[r, p] = c * vrp - s * vrq;
                v[r, q] = s * vrp + c * vrq;
            }
        }

        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (i, j) => a[i, i].CompareTo(a[j, j]));
        Vector3 Col(int col) => Vector3.Normalize(new Vector3((float)v[0, col], (float)v[1, col], (float)v[2, col]));
        minVec = Col(order[0]);
        midVec = Col(order[1]);
        maxVec = Col(order[2]);
    }

    private static PreparedPhoto? LoadAndPreparePhoto(string packagePath, bool isFace)
    {
        ImageResult decoded;
        try
        {
            using var stream = FileSystem.OpenAppPackageFileAsync(packagePath).GetAwaiter().GetResult();
            decoded = ImageResult.FromStream(stream, ColorComponents.RedGreenBlue);
        }
        catch
        {
            return null;
        }

        var w = decoded.Width;
        var h = decoded.Height;
        var rgb = decoded.Data;

        // Estimate solid background color from the 4 corners.
        double bgR = 0, bgG = 0, bgB = 0;
        var bgCnt = 0;
        var cSize = Math.Min(12, Math.Min(w, h) / 4);
        void SampleCorner(int x0, int y0)
        {
            for (var y = y0; y < y0 + cSize; y++)
            for (var x = x0; x < x0 + cSize; x++)
            {
                var o = (y * w + x) * 3;
                bgR += rgb[o]; bgG += rgb[o + 1]; bgB += rgb[o + 2];
                bgCnt++;
            }
        }
        SampleCorner(0, 0);
        SampleCorner(w - cSize, 0);
        SampleCorner(0, h - cSize);
        SampleCorner(w - cSize, h - cSize);
        var bR = (float)(bgR / Math.Max(1, bgCnt));
        var bG = (float)(bgG / Math.Max(1, bgCnt));
        var bB = (float)(bgB / Math.Max(1, bgCnt));

        // Foreground mask: erode 4px on hands/feet (3px on face) so dark silhouette rim shading
        // never smears across the sides of fingers, thumbs, toes, or ears during dilation!
        var fg = new byte[w * h];
        const float bgThreshSq = 15f * 15f;
        for (var i = 0; i < w * h; i++)
        {
            var o = i * 3;
            var dr = rgb[o] - bR;
            var dg = rgb[o + 1] - bG;
            var db = rgb[o + 2] - bB;
            fg[i] = (dr * dr + dg * dg + db * db) > bgThreshSq ? (byte)255 : (byte)0;
        }

        var topFrac = 0.061f;
        if (isFace)
        {
            var tx0 = (int)(w * 0.42f);
            var tx1 = (int)(w * 0.58f);
            for (var y = 0; y < h / 2; y++)
            {
                var row = y * w;
                var found = false;
                for (var x = tx0; x < tx1; x++)
                {
                    if (fg[row + x] != 0)
                    {
                        topFrac = y / (float)h;
                        found = true;
                        break;
                    }
                }
                if (found) break;
            }
        }

        var erodePasses = isFace ? 3 : 4;
        var tmpMask = new byte[w * h];
        for (var pass = 0; pass < erodePasses; pass++)
        {
            Array.Clear(tmpMask);
            for (var y = 1; y < h - 1; y++)
            {
                var row = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = row + x;
                    if (fg[idx] != 0 && fg[idx - 1] != 0 && fg[idx + 1] != 0 && fg[idx - w] != 0 && fg[idx + w] != 0)
                        tmpMask[idx] = 255;
                }
            }
            (fg, tmpMask) = (tmpMask, fg);
        }

        // Measure clean skin tone from central foreground pixels.
        double skR = 0, skG = 0, skB = 0;
        long skCnt = 0;
        var sx0 = (int)(w * (isFace ? 0.34f : 0.25f));
        var sx1 = (int)(w * (isFace ? 0.66f : 0.75f));
        var sy0 = (int)(h * (isFace ? 0.42f : 0.25f));
        var sy1 = (int)(h * (isFace ? 0.62f : 0.75f));
        for (var y = sy0; y < sy1; y += 2)
        {
            var row = y * w;
            for (var x = sx0; x < sx1; x += 2)
            {
                var idx = row + x;
                if (fg[idx] == 0) continue;
                var o = idx * 3;
                skR += rgb[o]; skG += rgb[o + 1]; skB += rgb[o + 2];
                skCnt++;
            }
        }
        var medianSkin = skCnt > 32
            ? new Vector3((float)(skR / skCnt), (float)(skG / skCnt), (float)(skB / skCnt))
            : new Vector3(218f, 158f, 126f);

        // Soft foreground alpha for face (so gaps between ear and neck fall back cleanly to skin).
        byte[] fgAlpha;
        if (isFace)
            fgAlpha = SeparableBoxBlurByte(fg, w, h, radius: 6);
        else
            fgAlpha = Array.Empty<byte>();

        // Fast 2-pass chamfer dilation outward (in-place on rgb + fg) — zero extra multi-MB arrays!
        var dilateIters = isFace ? 24 : 18;
        var nextRgb = new byte[rgb.Length];
        for (var iter = 0; iter < dilateIters; iter++)
        {
            Buffer.BlockCopy(rgb, 0, nextRgb, 0, rgb.Length);
            Buffer.BlockCopy(fg, 0, tmpMask, 0, fg.Length);
            var changed = false;

            for (var y = 1; y < h - 1; y++)
            {
                var row = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = row + x;
                    if (fg[idx] != 0) continue;

                    int ar = 0, ag = 0, ab = 0, cnt = 0;
                    if (fg[idx - 1] != 0) { var o = (idx - 1) * 3; ar += rgb[o]; ag += rgb[o + 1]; ab += rgb[o + 2]; cnt++; }
                    if (fg[idx + 1] != 0) { var o = (idx + 1) * 3; ar += rgb[o]; ag += rgb[o + 1]; ab += rgb[o + 2]; cnt++; }
                    if (fg[idx - w] != 0) { var o = (idx - w) * 3; ar += rgb[o]; ag += rgb[o + 1]; ab += rgb[o + 2]; cnt++; }
                    if (fg[idx + w] != 0) { var o = (idx + w) * 3; ar += rgb[o]; ag += rgb[o + 1]; ab += rgb[o + 2]; cnt++; }
                    if (cnt > 0)
                    {
                        var o = idx * 3;
                        nextRgb[o] = (byte)(ar / cnt);
                        nextRgb[o + 1] = (byte)(ag / cnt);
                        nextRgb[o + 2] = (byte)(ab / cnt);
                        tmpMask[idx] = 255;
                        changed = true;
                    }
                }
            }

            (rgb, nextRgb) = (nextRgb, rgb);
            (fg, tmpMask) = (tmpMask, fg);
            if (!changed) break;
        }

        return new PreparedPhoto(w, h, rgb, fgAlpha, medianSkin, topFrac);
    }

    private static Vector3 SampleTorsoSkinColor(LaboratoryCharacterTexture baseTex)
    {
        var w = baseTex.Width;
        var h = baseTex.Height;
        var px = baseTex.Pixels;
        double sr = 0, sg = 0, sb = 0;
        long cnt = 0;
        var x0 = (int)(w * 0.24f);
        var x1 = (int)(w * 0.50f);
        var y0 = (int)(h * 0.36f);
        var y1 = (int)(h * 0.64f);
        for (var y = y0; y < y1; y += 4)
        {
            var row = y * w * 4;
            for (var x = x0; x < x1; x += 4)
            {
                var o = row + x * 4;
                sr += px[o]; sg += px[o + 1]; sb += px[o + 2];
                cnt++;
            }
        }
        return cnt > 16
            ? new Vector3((float)(sr / cnt), (float)(sg / cnt), (float)(sb / cnt))
            : new Vector3(220f, 175f, 145f);
    }

    private static void ComputeToneScale(Vector3 targetBodySkin, Vector3 refPhotoSkin, out Vector3 toneScale, out bool isDarkSkin)
    {
        var baseLum = 0.299f * targetBodySkin.X + 0.587f * targetBodySkin.Y + 0.114f * targetBodySkin.Z;
        var packLum = MathF.Max(1f, 0.299f * refPhotoSkin.X + 0.587f * refPhotoSkin.Y + 0.114f * refPhotoSkin.Z);
        isDarkSkin = (baseLum / packLum) < 0.78f;
        var strength = isDarkSkin ? 0.94f : 0.60f;

        var rr = Math.Clamp(targetBodySkin.X / MathF.Max(1f, refPhotoSkin.X), 0.30f, 1.35f);
        var rg = Math.Clamp(targetBodySkin.Y / MathF.Max(1f, refPhotoSkin.Y), 0.28f, 1.35f);
        var rb = Math.Clamp(targetBodySkin.Z / MathF.Max(1f, refPhotoSkin.Z), 0.26f, 1.35f);
        toneScale = new Vector3(
            1f + (rr - 1f) * strength,
            1f + (rg - 1f) * strength,
            1f + (rb - 1f) * strength);
    }

    private static Vector3 ComputeHarmonizedTone(Vector3 targetBodySkin, Vector3 partSkin, bool isDarkSkin, float strength)
    {
        var rr = Math.Clamp(targetBodySkin.X / MathF.Max(1f, partSkin.X), 0.30f, 1.35f);
        var rg = Math.Clamp(targetBodySkin.Y / MathF.Max(1f, partSkin.Y), 0.28f, 1.35f);
        var rb = Math.Clamp(targetBodySkin.Z / MathF.Max(1f, partSkin.Z), 0.26f, 1.35f);
        var s = isDarkSkin ? 0.94f : strength;
        return new Vector3(
            1f + (rr - 1f) * s,
            1f + (rg - 1f) * s,
            1f + (rb - 1f) * s);
    }

    /// <summary>
    /// Direct single-pass UV triangle rasterizer + 3D orthographic photo projector for Head/Face.
    /// Zero posMap/nrmMap allocations!
    /// </summary>
    private static byte[] RasterizeAndProjectSingleView(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        PreparedPhoto photo,
        OrthoCamera cam,
        int width,
        int height,
        Vector3 toneScale,
        Vector3 refSkin,
        float headMaxY,
        out byte[] meta)
    {
        var baseColor = Vector3.Clamp(refSkin * toneScale, Vector3.Zero, new Vector3(255f));
        var pixels = new byte[width * height * 4];
        meta = new byte[width * height];

        var bR = (byte)baseColor.X;
        var bG = (byte)baseColor.Y;
        var bB = (byte)baseColor.Z;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = bR; pixels[i + 1] = bG; pixels[i + 2] = bB; pixels[i + 3] = 255;
        }

        var pos = sub.Positions;
        var nrm = sub.Normals;
        var uvs = sub.TextureCoordinates;
        var idx = sub.Indices;
        var wm1 = width - 1;
        var hm1 = height - 1;
        var pw = photo.Width;
        var ph = photo.Height;
        var prgb = photo.Rgb;
        var pfg = photo.FgAlpha;
        var hasFg = pfg.Length == pw * ph;
        var invHalf = 0.5f / cam.HalfExtent;

        for (var t = 0; t < idx.Length; t += 3)
        {
            var i0 = idx[t]; var i1 = idx[t + 1]; var i2 = idx[t + 2];
            var x0 = uvs[i0].X * wm1; var y0 = uvs[i0].Y * hm1;
            var x1 = uvs[i1].X * wm1; var y1 = uvs[i1].Y * hm1;
            var x2 = uvs[i2].X * wm1; var y2 = uvs[i2].Y * hm1;

            var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            var maxX = Math.Min(wm1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            var maxY = Math.Min(hm1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));

            var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (MathF.Abs(area) < 1e-6f) continue;
            var invArea = 1f / area;

            var p0 = pos[i0]; var p1 = pos[i1]; var p2 = pos[i2];
            var n0 = nrm[i0]; var n1 = nrm[i1]; var n2 = nrm[i2];

            for (var py = minY; py <= maxY; py++)
            {
                var gy = py + 0.5f;
                var row = py * width;
                for (var px = minX; px <= maxX; px++)
                {
                    var gx = px + 0.5f;
                    var w0 = ((x1 - gx) * (y2 - gy) - (x2 - gx) * (y1 - gy)) * invArea;
                    var w1 = ((x2 - gx) * (y0 - gy) - (x0 - gx) * (y2 - gy)) * invArea;
                    var w2 = 1f - w0 - w1;
                    if (w0 < -1e-3f || w1 < -1e-3f || w2 < -1e-3f) continue;

                    var p = p0 * w0 + p1 * w1 + p2 * w2;
                    var n = n0 * w0 + n1 * w1 + n2 * w2;
                    var lenSq = n.LengthSquared();
                    if (lenSq > 1e-10f) n /= MathF.Sqrt(lenSq);

                    var rel = p - cam.Origin;
                    var sx = (Vector3.Dot(rel, cam.AxisU) * invHalf + 0.5f) * (pw - 1);
                    var sy = (0.5f - Vector3.Dot(rel, cam.AxisV) * invHalf) * (ph - 1);
                    var nd = Vector3.Dot(n, cam.AxisD);

                    var edgeMargin = MathF.Min(MathF.Min(sx, (pw - 1) - sx), MathF.Min(sy, (ph - 1) - sy));
                    var fgConf = hasFg ? SampleBilinearByte(pfg, pw, ph, sx, sy) * (1f / 255f) : 1f;
                    var wProj = Smoothstep(-0.12f, 0.34f, nd) * Smoothstep(4f, 44f, edgeMargin) * fgConf;

                    var mottle = (((px * 197 + py * 353) & 31) - 15.5f) * 0.14f;
                    var col = baseColor + new Vector3(mottle, mottle * 0.85f, mottle * 0.75f);
                    if (wProj > 0.002f)
                    {
                        var sample = SampleBilinearRgb(prgb, pw, ph, sx, sy) * toneScale;
                        col = Vector3.Lerp(col, sample, wProj);
                    }

                    var cell = row + px;
                    var o = cell * 4;
                    var cr = (byte)Math.Clamp(col.X, 0f, 255f);
                    var cg = (byte)Math.Clamp(col.Y, 0f, 255f);
                    var cb = (byte)Math.Clamp(col.Z, 0f, 255f);
                    pixels[o] = cr; pixels[o + 1] = cg; pixels[o + 2] = cb; pixels[o + 3] = 255;

                    byte flags = MetaValid;
                    if (MathF.Abs(p.X) < 0.052f && n.Z > 0.45f && p.Y > headMaxY - 0.19f && p.Y < headMaxY - 0.05f)
                        flags |= MetaTZone;
                    if (MathF.Abs(p.X) < 0.040f && n.Z > 0.55f && p.Y > headMaxY - 0.21f && p.Y < headMaxY - 0.14f &&
                        (cr - 0.5f * (cg + cb)) > 25f)
                        flags |= MetaLip;
                    meta[cell] = flags;
                }
            }
        }

        DilateRgbaSeams(pixels, meta, width, height, passes: 5);
        return pixels;
    }

    /// <summary>
    /// Direct single-pass UV triangle rasterizer + dual-view 3D photo projector for Hands (dorsal+palm)
    /// and Feet (top+sole), mirroring -X onto +X seamlessly. Zero posMap/nrmMap allocations!
    /// </summary>
    private static byte[] RasterizeAndProjectDualView(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        PreparedPhoto? viewA,
        OrthoCamera camA,
        Vector3 toneA,
        PreparedPhoto? viewB,
        OrthoCamera camB,
        Vector3 toneB,
        int width,
        int height,
        bool isDarkSkin,
        Vector3 refSkin,
        out byte[] meta)
    {
        var baseColor = Vector3.Clamp(refSkin * toneA, Vector3.Zero, new Vector3(255f));
        var refLum = 0.299f * refSkin.X + 0.587f * refSkin.Y + 0.114f * refSkin.Z;
        var pixels = new byte[width * height * 4];
        meta = new byte[width * height];

        var bR = (byte)baseColor.X;
        var bG = (byte)baseColor.Y;
        var bB = (byte)baseColor.Z;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = bR; pixels[i + 1] = bG; pixels[i + 2] = bB; pixels[i + 3] = 255;
        }

        var pos = sub.Positions;
        var nrm = sub.Normals;
        var uvs = sub.TextureCoordinates;
        var idx = sub.Indices;
        var wm1 = width - 1;
        var hm1 = height - 1;
        var invHalfA = 0.5f / camA.HalfExtent;
        var invHalfB = 0.5f / camB.HalfExtent;

        for (var t = 0; t < idx.Length; t += 3)
        {
            var i0 = idx[t]; var i1 = idx[t + 1]; var i2 = idx[t + 2];
            var x0 = uvs[i0].X * wm1; var y0 = uvs[i0].Y * hm1;
            var x1 = uvs[i1].X * wm1; var y1 = uvs[i1].Y * hm1;
            var x2 = uvs[i2].X * wm1; var y2 = uvs[i2].Y * hm1;

            var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            var maxX = Math.Min(wm1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            var maxY = Math.Min(hm1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));

            var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (MathF.Abs(area) < 1e-6f) continue;
            var invArea = 1f / area;

            var p0 = pos[i0]; var p1 = pos[i1]; var p2 = pos[i2];
            var n0 = nrm[i0]; var n1 = nrm[i1]; var n2 = nrm[i2];

            for (var py = minY; py <= maxY; py++)
            {
                var gy = py + 0.5f;
                var row = py * width;
                for (var px = minX; px <= maxX; px++)
                {
                    var gx = px + 0.5f;
                    var w0 = ((x1 - gx) * (y2 - gy) - (x2 - gx) * (y1 - gy)) * invArea;
                    var w1 = ((x2 - gx) * (y0 - gy) - (x0 - gx) * (y2 - gy)) * invArea;
                    var w2 = 1f - w0 - w1;
                    if (w0 < -1e-3f || w1 < -1e-3f || w2 < -1e-3f) continue;

                    var p = p0 * w0 + p1 * w1 + p2 * w2;
                    var n = n0 * w0 + n1 * w1 + n2 * w2;
                    var lenSq = n.LengthSquared();
                    if (lenSq > 1e-10f) n /= MathF.Sqrt(lenSq);

                    if (p.X < 0f)
                    {
                        p.X = -p.X;
                        n.X = -n.X;
                    }

                    var acc = Vector3.Zero;
                    var wSum = 0f;

                    if (viewA != null)
                    {
                        var rel = p - camA.Origin;
                        var sx = (Vector3.Dot(rel, camA.AxisU) * invHalfA + 0.5f) * (viewA.Width - 1);
                        var sy = (0.5f - Vector3.Dot(rel, camA.AxisV) * invHalfA) * (viewA.Height - 1);
                        var margin = MathF.Min(MathF.Min(sx, (viewA.Width - 1) - sx), MathF.Min(sy, (viewA.Height - 1) - sy));
                        var w = Smoothstep(-0.18f, 0.35f, Vector3.Dot(n, camA.AxisD)) * Smoothstep(2f, 28f, margin);
                        if (w > 0.002f)
                        {
                            var raw = SampleBilinearRgb(viewA.Rgb, viewA.Width, viewA.Height, sx, sy);
                            var sc = isDarkSkin ? ApplyDarkSkinPalmNailLift(raw, toneA, refLum) : toneA;
                            acc += raw * sc * w;
                            wSum += w;
                        }
                    }

                    if (viewB != null)
                    {
                        var rel = p - camB.Origin;
                        var sx = (Vector3.Dot(rel, camB.AxisU) * invHalfB + 0.5f) * (viewB.Width - 1);
                        var sy = (0.5f - Vector3.Dot(rel, camB.AxisV) * invHalfB) * (viewB.Height - 1);
                        var margin = MathF.Min(MathF.Min(sx, (viewB.Width - 1) - sx), MathF.Min(sy, (viewB.Height - 1) - sy));
                        var w = Smoothstep(-0.18f, 0.35f, Vector3.Dot(n, camB.AxisD)) * Smoothstep(2f, 28f, margin);
                        if (w > 0.002f)
                        {
                            var raw = SampleBilinearRgb(viewB.Rgb, viewB.Width, viewB.Height, sx, sy);
                            var sc = isDarkSkin ? ApplyDarkSkinPalmNailLift(raw, toneB, refLum) : toneB;
                            acc += raw * sc * w;
                            wSum += w;
                        }
                    }

                    var col = wSum > 0.02f
                        ? Vector3.Lerp(baseColor, acc / wSum, Math.Clamp(wSum, 0f, 1f))
                        : baseColor;

                    var cell = row + px;
                    var o = cell * 4;
                    pixels[o] = (byte)Math.Clamp(col.X, 0f, 255f);
                    pixels[o + 1] = (byte)Math.Clamp(col.Y, 0f, 255f);
                    pixels[o + 2] = (byte)Math.Clamp(col.Z, 0f, 255f);
                    pixels[o + 3] = 255;

                    byte flags = MetaValid;
                    if (n.Y > 0.15f) flags |= MetaDorsal;
                    else if (n.Y < -0.25f) flags |= MetaPalmSole;
                    meta[cell] = flags;
                }
            }
        }

        DilateRgbaSeams(pixels, meta, width, height, passes: 5);
        return pixels;
    }

    private static void EnhanceAlbedoMicroClarity(byte[] rgba, byte[] meta, int width, int height, float strength)
    {
        // On Low/Medium (no normal maps), a gentle unsharp clarity pass makes pores, knuckle creases,
        // palm lines, fingernails, and toenails visibly sharp even with fast diffuse lighting!
        var lum = ExtractLuminanceByte(rgba, width, height);
        var blurred = SeparableBoxBlurByte(lum, width, height, radius: 2);
        var count = width * height;
        for (var i = 0; i < count; i++)
        {
            if ((meta[i] & MetaValid) == 0) continue;
            var diff = (lum[i] - blurred[i]) * strength;
            var boost = Math.Clamp(diff, -18f, 18f);
            var o = i * 4;
            rgba[o] = (byte)Math.Clamp(rgba[o] + boost, 0f, 255f);
            rgba[o + 1] = (byte)Math.Clamp(rgba[o + 1] + boost, 0f, 255f);
            rgba[o + 2] = (byte)Math.Clamp(rgba[o + 2] + boost, 0f, 255f);
        }
    }

    private static Vector3 ApplyDarkSkinPalmNailLift(Vector3 rawRgb, Vector3 baseScale, float refLum)
    {
        var lum = 0.299f * rawRgb.X + 0.587f * rawRgb.Y + 0.114f * rawRgb.Z;
        var lift = Math.Clamp((lum - refLum * 0.94f) / MathF.Max(1f, refLum * 0.26f), 0f, 1f);
        if (lift <= 0.01f)
            return baseScale;

        var boost = 1f + lift * 0.36f;
        return new Vector3(
            MathF.Min(1f, baseScale.X * boost),
            MathF.Min(1f, baseScale.Y * boost),
            MathF.Min(1f, baseScale.Z * boost));
    }

    private static LaboratoryCharacterTexture PatchBodyCollarFromFace(
        LaboratoryCharacterTexture baseTex,
        LaboratoryCharacterModel.SkinnedPrimitiveRaw bodyPrimitive,
        List<uint> bodyTris,
        PreparedPhoto facePhoto,
        OrthoCamera faceCam,
        Vector3 toneScale)
    {
        var w = baseTex.Width;
        var h = baseTex.Height;
        var outPixels = new byte[baseTex.Pixels.Length];
        Buffer.BlockCopy(baseTex.Pixels, 0, outPixels, 0, outPixels.Length);

        var pos = bodyPrimitive.Positions;
        var nrm = bodyPrimitive.Normals;
        var uvs = bodyPrimitive.TextureCoordinates;
        var pw = facePhoto.Width;
        var ph = facePhoto.Height;
        var prgb = facePhoto.Rgb;
        var pfg = facePhoto.FgAlpha;
        var hasFg = pfg.Length == pw * ph;
        var invHalf = 0.5f / faceCam.HalfExtent;

        for (var i = 0; i < bodyTris.Count; i += 3)
        {
            var i0 = bodyTris[i]; var i1 = bodyTris[i + 1]; var i2 = bodyTris[i + 2];
            var uv0 = uvs[i0]; var uv1 = uvs[i1]; var uv2 = uvs[i2];

            if (uv0.Y < 0.78f && uv1.Y < 0.78f && uv2.Y < 0.78f) continue;
            if (uv0.X < 0.20f || uv0.X > 0.56f) continue;

            var x0 = uv0.X * (w - 1); var y0 = uv0.Y * (h - 1);
            var x1 = uv1.X * (w - 1); var y1 = uv1.Y * (h - 1);
            var x2 = uv2.X * (w - 1); var y2 = uv2.Y * (h - 1);

            var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            var maxX = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            var maxY = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
            var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (MathF.Abs(area) < 1e-6f) continue;
            var invArea = 1f / area;

            var p0 = pos[i0]; var p1 = pos[i1]; var p2 = pos[i2];
            var n0 = nrm[i0]; var n1 = nrm[i1]; var n2 = nrm[i2];

            for (var py = minY; py <= maxY; py++)
            {
                var gy = py + 0.5f;
                var row = py * w * 4;
                for (var px = minX; px <= maxX; px++)
                {
                    var gx = px + 0.5f;
                    var w0 = ((x1 - gx) * (y2 - gy) - (x2 - gx) * (y1 - gy)) * invArea;
                    var w1 = ((x2 - gx) * (y0 - gy) - (x0 - gx) * (y2 - gy)) * invArea;
                    var w2 = 1f - w0 - w1;
                    if (w0 < -1e-3f || w1 < -1e-3f || w2 < -1e-3f) continue;

                    var p = p0 * w0 + p1 * w1 + p2 * w2;
                    var n = Vector3.Normalize(n0 * w0 + n1 * w1 + n2 * w2);
                    var rel = p - faceCam.Origin;
                    var sx = (Vector3.Dot(rel, faceCam.AxisU) * invHalf + 0.5f) * (pw - 1);
                    var sy = (0.5f - Vector3.Dot(rel, faceCam.AxisV) * invHalf) * (ph - 1);
                    var margin = MathF.Min(MathF.Min(sx, (pw - 1) - sx), MathF.Min(sy, (ph - 1) - sy));
                    var fgConf = hasFg ? SampleBilinearByte(pfg, pw, ph, sx, sy) * (1f / 255f) : 1f;
                    var blend = Smoothstep(0.05f, 0.42f, Vector3.Dot(n, faceCam.AxisD)) * Smoothstep(4f, 48f, margin) * fgConf;
                    if (blend <= 0.01f) continue;

                    var sample = SampleBilinearRgb(prgb, pw, ph, sx, sy) * toneScale;
                    var o = row + px * 4;
                    var inv = 1f - blend;
                    outPixels[o] = (byte)Math.Clamp(outPixels[o] * inv + sample.X * blend, 0f, 255f);
                    outPixels[o + 1] = (byte)Math.Clamp(outPixels[o + 1] * inv + sample.Y * blend, 0f, 255f);
                    outPixels[o + 2] = (byte)Math.Clamp(outPixels[o + 2] * inv + sample.Z * blend, 0f, 255f);
                }
            }
        }

        return baseTex with { Pixels = outPixels };
    }

    private static LaboratoryCharacterModel.SkinnedPrimitiveRaw CreateRegionPrimitive(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        string texBaseName,
        byte[] albedoPixels,
        byte[] meta,
        int width,
        int height,
        BodyRegion region,
        SkinProfile profile,
        GraphicsQualitySettings quality,
        List<LaboratoryCharacterTexture> textureList)
    {
        var albedoName = $"{texBaseName}_albedo";
        textureList.Add(new LaboratoryCharacterTexture(albedoName, width, height, albedoPixels, HasTransparency: false));

        string? normalName = null;
        string? mrName = null;
        string? aoName = null;
        var normalScale = 1.0f;
        var roughnessFactor = 0.52f;
        var aoStrength = 1.0f;

        if (quality.UseNormalMaps || quality.UsePbrMaps)
        {
            // Keep Normal at crisp resolution (capped at 1024 on Android to avoid VRAM OOM),
            // and synthesize low-frequency Roughness & AO maps at compact half resolution (4x less RAM/VRAM!).
            var normW = width;
            var normH = height;
#if ANDROID
            if (normW > 1024) { normW >>= 1; normH >>= 1; }
            if (normH > 1024) { normW >>= 1; normH >>= 1; }
#endif
            var pbrW = Math.Max(256, normW >> 1);
            var pbrH = Math.Max(128, normH >> 1);

            var lum = ExtractLuminanceByte(albedoPixels, width, height);

            if (quality.UseNormalMaps)
            {
                var normLum = (normW == width && normH == height) ? lum : DownsampleByte(lum, width, height, normW, normH);
                var normalPixels = SynthesizeCompactNormalMap(normLum, normW, normH, profile);
                normalName = $"{texBaseName}_normal";
                normalScale = profile == SkinProfile.Male ? 0.90f : 0.76f;
                textureList.Add(new LaboratoryCharacterTexture(normalName, normW, normH, normalPixels, HasTransparency: false));
            }

            if (quality.UsePbrMaps)
            {
                var pbrLum = (pbrW == width && pbrH == height) ? lum : DownsampleByte(lum, width, height, pbrW, pbrH);
                var pbrMeta = (pbrW == width && pbrH == height) ? meta : DownsampleMetaOr(meta, width, height, pbrW, pbrH);
                SynthesizeCompactMrAndAo(pbrLum, pbrMeta, pbrW, pbrH, region, profile, out var mrPixels, out var aoPixels);

                mrName = $"{texBaseName}_mr";
                roughnessFactor = 1.0f;
                textureList.Add(new LaboratoryCharacterTexture(mrName, pbrW, pbrH, mrPixels, HasTransparency: false));

                aoName = $"{texBaseName}_ao";
                aoStrength = 0.65f;
                textureList.Add(new LaboratoryCharacterTexture(aoName, pbrW, pbrH, aoPixels, HasTransparency: false));
            }
        }

        return sub with
        {
            Texture = albedoName,
            NormalTexture = normalName,
            NormalScale = normalScale,
            MetallicRoughnessTexture = mrName,
            RoughnessFactor = roughnessFactor,
            MetallicFactor = 0.0f,
            OcclusionTexture = aoName,
            OcclusionStrength = aoStrength,
            SurfaceKind = LaboratorySurfaceKind.Skin
        };
    }

    private static byte[] SynthesizeCompactNormalMap(byte[] lum, int width, int height, SkinProfile profile)
    {
        var blurFine = SeparableBoxBlurByte(lum, width, height, radius: 1);
        var blurMed = SeparableBoxBlurByte(lum, width, height, radius: 4);
        var normal = new byte[width * height * 4];
        var strength = (profile == SkinProfile.Male ? 4.2f : 3.4f) * (1f / 255f);
        var poreAmp = profile == SkinProfile.Male ? 3.2f : 2.1f;

        float SampleHeight(int x, int y)
        {
            var i = y * width + x;
            var hpFine = Math.Clamp((float)(lum[i] - blurFine[i]), -20f, 20f);
            var hpMed = Math.Clamp((float)(blurFine[i] - blurMed[i]), -26f, 26f);
            var hVal = (uint)(x * 374761393 + y * 668265263);
            hVal = (hVal ^ (hVal >> 13)) * 1274126177u;
            var pore = (((hVal >> 16) & 0xFF) * (1f / 255f) - 0.5f) * poreAmp;
            return hpFine * 1.25f + hpMed * 0.70f + pore;
        }

        for (var y = 0; y < height; y++)
        {
            var ym = Math.Max(0, y - 1);
            var yp = Math.Min(height - 1, y + 1);
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var xm = Math.Max(0, x - 1);
                var xp = Math.Min(width - 1, x + 1);
                var gx = (SampleHeight(xp, y) - SampleHeight(xm, y)) * 0.5f;
                var gy = (SampleHeight(x, yp) - SampleHeight(x, ym)) * 0.5f;
                var nx = -gx * strength;
                var ny = -gy * strength;
                const float nz = 1f;
                var inv = 1f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                var o = (row + x) * 4;
                normal[o] = (byte)Math.Clamp((nx * inv * 0.5f + 0.5f) * 255f, 0f, 255f);
                normal[o + 1] = (byte)Math.Clamp((ny * inv * 0.5f + 0.5f) * 255f, 0f, 255f);
                normal[o + 2] = (byte)Math.Clamp((nz * inv * 0.5f + 0.5f) * 255f, 0f, 255f);
                normal[o + 3] = 255;
            }
        }

        return normal;
    }

    private static void SynthesizeCompactMrAndAo(
        byte[] lum,
        byte[] meta,
        int width,
        int height,
        BodyRegion region,
        SkinProfile profile,
        out byte[] mrRgba,
        out byte[] aoRgba)
    {
        var blurFine = SeparableBoxBlurByte(lum, width, height, radius: 1);
        var blurBroad = SeparableBoxBlurByte(lum, width, height, radius: 6);
        var count = width * height;
        mrRgba = new byte[count * 4];
        aoRgba = new byte[count * 4];

        var baseRough = profile == SkinProfile.Male ? 0.51f : 0.47f;
        var lipRough = profile == SkinProfile.Female ? 0.31f : 0.36f;

        for (var i = 0; i < count; i++)
        {
            var r = baseRough;
            var flags = meta[i];
            if ((flags & MetaValid) != 0)
            {
                if (region == BodyRegion.Head)
                {
                    if ((flags & MetaTZone) != 0) r -= 0.07f;
                    if ((flags & MetaLip) != 0) r = lipRough;
                }
                else
                {
                    if ((flags & MetaDorsal) != 0 && (lum[i] - blurBroad[i]) > 8)
                        r = 0.22f;
                    else if ((flags & MetaPalmSole) != 0)
                        r += 0.09f;
                }
            }

            var hp = Math.Clamp((lum[i] - blurFine[i]) * (1f / 255f), -0.06f, 0.06f);
            r = Math.Clamp(r - hp * 0.45f, 0.18f, 0.78f);

            var o = i * 4;
            mrRgba[o] = 255;
            mrRgba[o + 1] = (byte)(r * 255f);
            mrRgba[o + 2] = 0;
            mrRgba[o + 3] = 255;

            var cavity = Math.Clamp((blurBroad[i] - lum[i]) * (2.1f / 255f), 0f, 0.40f);
            var aoByte = (byte)Math.Clamp((1f - cavity * 0.72f) * 255f, 148f, 255f);
            aoRgba[o] = aoByte;
            aoRgba[o + 1] = aoByte;
            aoRgba[o + 2] = aoByte;
            aoRgba[o + 3] = 255;
        }
    }

    private static LaboratoryCharacterTexture DownsampleRgbaTexture(LaboratoryCharacterTexture src, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH * 4];
        var stepX = (float)src.Width / dstW;
        var stepY = (float)src.Height / dstH;
        for (var y = 0; y < dstH; y++)
        {
            var sy0 = Math.Clamp((int)MathF.Floor(y * stepY), 0, src.Height - 1);
            var sy1 = Math.Clamp((int)MathF.Ceiling((y + 1) * stepY), sy0 + 1, src.Height);
            for (var x = 0; x < dstW; x++)
            {
                var sx0 = Math.Clamp((int)MathF.Floor(x * stepX), 0, src.Width - 1);
                var sx1 = Math.Clamp((int)MathF.Ceiling((x + 1) * stepX), sx0 + 1, src.Width);
                int r = 0, g = 0, b = 0, a = 0, cnt = 0;
                for (var sy = sy0; sy < sy1; sy++)
                {
                    var row = sy * src.Width * 4;
                    for (var sx = sx0; sx < sx1; sx++)
                    {
                        var o = row + sx * 4;
                        r += src.Pixels[o]; g += src.Pixels[o + 1]; b += src.Pixels[o + 2]; a += src.Pixels[o + 3];
                        cnt++;
                    }
                }
                var d = (y * dstW + x) * 4;
                dst[d] = (byte)(r / cnt);
                dst[d + 1] = (byte)(g / cnt);
                dst[d + 2] = (byte)(b / cnt);
                dst[d + 3] = (byte)(a / cnt);
            }
        }
        return new LaboratoryCharacterTexture(src.Name, dstW, dstH, dst, src.HasTransparency);
    }

    private static byte[] ExtractLuminanceByte(byte[] rgba, int width, int height)
    {
        var count = width * height;
        var lum = new byte[count];
        for (var i = 0; i < count; i++)
        {
            var o = i * 4;
            lum[i] = (byte)((rgba[o] * 77 + rgba[o + 1] * 150 + rgba[o + 2] * 29) >> 8);
        }
        return lum;
    }

    private static byte[] DownsampleByte(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH];
        var sxStep = srcW / dstW;
        var syStep = srcH / dstH;
        var area = Math.Max(1, sxStep * syStep);
        for (var y = 0; y < dstH; y++)
        {
            var sy0 = y * syStep;
            var dRow = y * dstW;
            for (var x = 0; x < dstW; x++)
            {
                var sx0 = x * sxStep;
                var sum = 0;
                for (var dy = 0; dy < syStep; dy++)
                {
                    var sRow = (sy0 + dy) * srcW + sx0;
                    for (var dx = 0; dx < sxStep; dx++)
                        sum += src[sRow + dx];
                }
                dst[dRow + x] = (byte)(sum / area);
            }
        }
        return dst;
    }

    private static byte[] DownsampleMetaOr(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH];
        var sxStep = srcW / dstW;
        var syStep = srcH / dstH;
        for (var y = 0; y < dstH; y++)
        {
            var sy0 = y * syStep;
            var dRow = y * dstW;
            for (var x = 0; x < dstW; x++)
            {
                var sx0 = x * sxStep;
                byte combined = 0;
                for (var dy = 0; dy < syStep; dy++)
                {
                    var sRow = (sy0 + dy) * srcW + sx0;
                    for (var dx = 0; dx < sxStep; dx++)
                        combined |= src[sRow + dx];
                }
                dst[dRow + x] = combined;
            }
        }
        return dst;
    }

    private static byte[] SeparableBoxBlurByte(byte[] src, int width, int height, int radius)
    {
        var tmp = new byte[src.Length];
        var dst = new byte[src.Length];
        var span = 2 * radius + 1;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var sum = 0;
            for (var dx = -radius; dx <= radius; dx++)
                sum += src[row + Math.Clamp(dx, 0, width - 1)];
            tmp[row] = (byte)(sum / span);
            for (var x = 1; x < width; x++)
            {
                sum += src[row + Math.Clamp(x + radius, 0, width - 1)] - src[row + Math.Clamp(x - radius - 1, 0, width - 1)];
                tmp[row + x] = (byte)(sum / span);
            }
        }

        for (var x = 0; x < width; x++)
        {
            var sum = 0;
            for (var dy = -radius; dy <= radius; dy++)
                sum += tmp[Math.Clamp(dy, 0, height - 1) * width + x];
            dst[x] = (byte)(sum / span);
            for (var y = 1; y < height; y++)
            {
                sum += tmp[Math.Clamp(y + radius, 0, height - 1) * width + x] - tmp[Math.Clamp(y - radius - 1, 0, height - 1) * width + x];
                dst[y * width + x] = (byte)(sum / span);
            }
        }

        return dst;
    }

    private static void DilateRgbaSeams(byte[] rgba, byte[] meta, int width, int height, int passes)
    {
        var validA = new byte[meta.Length];
        for (var i = 0; i < meta.Length; i++)
            validA[i] = (byte)(meta[i] & MetaValid);
        var validB = new byte[meta.Length];
        var next = new byte[rgba.Length];

        for (var p = 0; p < passes; p++)
        {
            Buffer.BlockCopy(rgba, 0, next, 0, rgba.Length);
            Buffer.BlockCopy(validA, 0, validB, 0, validA.Length);
            var changed = false;

            for (var y = 1; y < height - 1; y++)
            {
                var row = y * width;
                for (var x = 1; x < width - 1; x++)
                {
                    var idx = row + x;
                    if (validA[idx] != 0) continue;

                    int ar = 0, ag = 0, ab = 0, cnt = 0;
                    if (validA[idx - 1] != 0) { var o = (idx - 1) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (validA[idx + 1] != 0) { var o = (idx + 1) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (validA[idx - width] != 0) { var o = (idx - width) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (validA[idx + width] != 0) { var o = (idx + width) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (cnt > 0)
                    {
                        var o = idx * 4;
                        next[o] = (byte)(ar / cnt);
                        next[o + 1] = (byte)(ag / cnt);
                        next[o + 2] = (byte)(ab / cnt);
                        next[o + 3] = 255;
                        validB[idx] = MetaValid;
                        changed = true;
                    }
                }
            }

            Buffer.BlockCopy(next, 0, rgba, 0, rgba.Length);
            (validA, validB) = (validB, validA);
            if (!changed) break;
        }
    }

    private static Vector3 SampleBilinearRgb(byte[] rgb, int width, int height, float sx, float sy)
    {
        var x = Math.Clamp(sx, 0f, width - 1.001f);
        var y = Math.Clamp(sy, 0f, height - 1.001f);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = x - x0;
        var fy = y - y0;
        var fx0 = 1f - fx;
        var fy0 = 1f - fy;

        var o00 = (y0 * width + x0) * 3;
        var o10 = (y0 * width + x1) * 3;
        var o01 = (y1 * width + x0) * 3;
        var o11 = (y1 * width + x1) * 3;

        var w00 = fx0 * fy0;
        var w10 = fx * fy0;
        var w01 = fx0 * fy;
        var w11 = fx * fy;

        return new Vector3(
            rgb[o00] * w00 + rgb[o10] * w10 + rgb[o01] * w01 + rgb[o11] * w11,
            rgb[o00 + 1] * w00 + rgb[o10 + 1] * w10 + rgb[o01 + 1] * w01 + rgb[o11 + 1] * w11,
            rgb[o00 + 2] * w00 + rgb[o10 + 2] * w10 + rgb[o01 + 2] * w01 + rgb[o11 + 2] * w11);
    }

    private static float SampleBilinearByte(byte[] data, int width, int height, float sx, float sy)
    {
        var x = Math.Clamp(sx, 0f, width - 1.001f);
        var y = Math.Clamp(sy, 0f, height - 1.001f);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = x - x0;
        var fy = y - y0;
        var fx0 = 1f - fx;
        var fy0 = 1f - fy;

        return data[y0 * width + x0] * (fx0 * fy0)
             + data[y0 * width + x1] * (fx * fy0)
             + data[y1 * width + x0] * (fx0 * fy)
             + data[y1 * width + x1] * (fx * fy);
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float FindMaxY(Vector3[] positions)
    {
        var max = float.NegativeInfinity;
        for (var i = 0; i < positions.Length; i++)
        {
            if (positions[i].Y > max)
                max = positions[i].Y;
        }
        return float.IsFinite(max) ? max : 1.75f;
    }
}
